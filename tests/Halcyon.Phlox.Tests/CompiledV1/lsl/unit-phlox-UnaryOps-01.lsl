
                    integer f(integer i) {i++; return i;}
                    integer i;
                    integer j = !i;
                    integer k = 0;
                    integer l = ~k;
                    integer m = !f(1);
                    integer n = ++k;
                    
                    g() {
                        k = !j;
                        integer l = k++;
                        i++;
                    }
                            default { state_entry() {} }
                    