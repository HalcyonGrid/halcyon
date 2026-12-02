
                    integer f(integer i) {i++; return i;}
                    float g() {
                        if (1) {
                            return 1.1;
                        }
                        else {
                            return 2;
                        }
                    }

                    float h() {
                        if (FALSE) return 9;
                        if (TRUE) {
                            if (f(1) == 1) {
                                return 7;
                            }
                            
                            return 4;                            
                        } else {
                            if (f(2) == 5) {
                                return 8;
                            } else {
                                return 9;
                            }
                        }
                    }

                    default { state_entry() {} }
                    