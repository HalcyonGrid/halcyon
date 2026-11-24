
                    integer i = 4;
                    float f;
                    string s = ((string)4);
                    
                    integer f(integer i) {
                        return 0;
                    }

                    func() {
                        i = (integer)f;
                        f = i;
                        s = (string)f;
                        vector v = (vector)"<1,1,1,1>";
                    }

                    default { state_entry() {} }
                         
                    